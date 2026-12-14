using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using QuickScan.Services;
using Windows.Graphics.Imaging;

namespace QuickScan;

/// <summary>摄像头扫码窗口：预览 + 实时解码，识别成功或取消时关闭并返回结果。</summary>
public sealed partial class CameraScanWindow : Window
{
    private readonly CameraScanner _scanner;
    private readonly TaskCompletionSource<string?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _watchdog;

    private SoftwareBitmapSource? _previewSource;
    private bool _started;
    private bool _finished;
    private bool _previewBusy;
    private int _watchdogTicks;

    public CameraScanWindow()
    {
        InitializeComponent();

        Title = "摄像头扫码";
        WindowHelper.Resize(this, 900, 640);

        _scanner = new CameraScanner(DispatcherQueue);
        _scanner.PreviewFrameReady += OnPreviewFrame;
        _scanner.CodeDetected += OnCodeDetected;
        _scanner.Diagnostics += OnDiagnostics;

        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchdog.Tick += OnWatchdogTick;

        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
    }

    /// <summary>识别到的文本；窗口被关闭/取消时返回 null。</summary>
    public Task<string?> Result => _completion.Task;

    private async void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_started) return;
        _started = true;

        try
        {
            StatusText.Text = "正在启动摄像头…";
            await _scanner.StartAsync();
            StatusText.Text = "把二维码对准摄像头";
            _watchdog.Start();
        }
        catch (Exception ex)
        {
            AppLog.Write("CameraStart", ex);
            StatusText.Text = "摄像头打开失败：" + ex.Message;
            DiagText.Text = "若其它程序（会议/直播软件）正占用摄像头，先关掉它再试。";
        }
    }

    private void OnWatchdogTick(object? sender, object e)
    {
        if (_scanner.FramesReceived > 0)
        {
            _watchdog.Stop();
            return;
        }

        _watchdogTicks++;
        if (_watchdogTicks < 3) return;

        _watchdog.Stop();
        StatusText.Text = "摄像头已连接，但一帧画面都没收到。";
        DiagText.Text = "常见原因：被其它程序独占、驱动异常、或系统相机权限未放开。";
    }

    private void OnDiagnostics(string text)
    {
        if (_finished) return;
        DiagText.Text = text;
    }

    private async void OnPreviewFrame(SoftwareBitmap bitmap)
    {
        // 上一帧还在上传就丢掉这帧，避免 SoftwareBitmapSource 并发报错
        if (_previewBusy || _finished)
        {
            bitmap.Dispose();
            return;
        }

        _previewBusy = true;
        SoftwareBitmap? converted = null;
        try
        {
            // 关键：摄像头帧可能是 NV12/YUY2，XAML 只认 Bgra8，不转就是纯黑
            converted = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                ? bitmap
                : SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

            _previewSource ??= new SoftwareBitmapSource();
            if (!ReferenceEquals(PreviewImage.Source, _previewSource))
            {
                PreviewImage.Source = _previewSource;
            }
            await _previewSource.SetBitmapAsync(converted);
        }
        catch (Exception ex)
        {
            AppLog.Write("CameraPreviewUI", ex);
            if (DiagText.Text.Length == 0)
            {
                DiagText.Text = "预览渲染失败：" + ex.Message;
            }
        }
        finally
        {
            if (!ReferenceEquals(converted, bitmap))
            {
                converted?.Dispose();
            }
            bitmap.Dispose();
            _previewBusy = false;
        }
    }

    private void OnCodeDetected(string text)
    {
        DispatcherQueue.TryEnqueue(() => _ = HandleCodeDetectedAsync(text));
    }

    private async Task HandleCodeDetectedAsync(string text)
    {
        if (_finished) return;
        _finished = true;

        StatusText.Text = "识别成功，正在处理…";
        _watchdog.Stop();

        try
        {
            await _scanner.StopAsync();
        }
        catch (Exception ex)
        {
            AppLog.Write("CameraStopOnHit", ex);
        }

        _completion.TrySetResult(text);
        Close();
    }

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _finished = true;
        _watchdog.Stop();

        try
        {
            _scanner.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Write("CameraDispose", ex);
        }
        _completion.TrySetResult(null);
    }
}