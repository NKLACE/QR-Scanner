using Microsoft.UI.Dispatching;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

namespace QuickScan.Services;

/// <summary>
/// 摄像头实时扫码：MediaCapture + MediaFrameReader（CPU 内存），
/// 按频率抽帧做 ZXing 解码，识别到第一张码就抛 CodeDetected。
/// 内部会统计「收帧数 / 解码数 / 实测像素格式」，通过 Diagnostics 事件暴露给界面，
/// 方便一眼看出是没收到画面还是解码失败。
/// </summary>
public sealed class CameraScanner : IDisposable
{
    // 每 N 帧刷新一次预览（30fps / 5 ≈ 6fps，够看又省 CPU）
    private const int PreviewFrameInterval = 5;

    // 每 N 帧解码一次
    private const int DecodeFrameInterval = 2;

    // 每 N 帧刷一次诊断信息
    private const int DiagnosticsInterval = 30;

    private readonly DispatcherQueue? _dispatcher;
    private readonly object _gate = new();

    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private byte[] _pixels = Array.Empty<byte>();
    private int _frameCount;
    private int _decodeCount;
    private int _decoding;
    private volatile bool _stopping;
    private string _sourceInfo = "未知格式";
    private string _frameInfo = "未收到帧";
    private string? _lastError;

    public CameraScanner(DispatcherQueue? dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// <summary>预览帧。订阅方负责 Dispose 传入的 SoftwareBitmap。</summary>
    public event Action<SoftwareBitmap>? PreviewFrameReady;

    /// <summary>识别到码（在采集线程上触发，注意自己切回 UI 线程）。</summary>
    public event Action<string>? CodeDetected;

    /// <summary>运行状况文本，用于在界面上显示诊断信息。</summary>
    public event Action<string>? Diagnostics;

    public int FramesReceived => _frameCount;

    public bool IsRunning => _reader != null;

    public async Task StartAsync()
    {
        _stopping = false;

        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        if (devices.Count == 0)
        {
            throw new InvalidOperationException("未检测到摄像头设备。");
        }

        var camera = devices.FirstOrDefault(d => d.EnclosureLocation?.Panel == Panel.Front) ?? devices[0];

        var capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            VideoDeviceId = camera.Id,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            SharingMode = MediaCaptureSharingMode.ExclusiveControl
        });

        var source = capture.FrameSources.Values
                         .FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                     ?? capture.FrameSources.Values.FirstOrDefault()
                     ?? throw new InvalidOperationException("摄像头没有可用的视频源。");

        // 1280 宽左右解码最快、识别率也够
        var format = source.SupportedFormats
            .Where(f => f.VideoFormat.Width > 0)
            .OrderBy(f => Math.Abs(f.VideoFormat.Width - 1280))
            .FirstOrDefault();
        if (format != null)
        {
            await source.SetFormatAsync(format);
            _sourceInfo = $"{format.VideoFormat.Width}×{format.VideoFormat.Height} {format.Subtype}";
        }
        else
        {
            _sourceInfo = $"{camera.Name}（未指定格式）";
        }

        var reader = format?.Subtype is { Length: > 0 } subtype
            ? await capture.CreateFrameReaderAsync(source, subtype)
            : await capture.CreateFrameReaderAsync(source);
        reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        reader.FrameArrived += OnFrameArrived;
        await reader.StartAsync();

        lock (_gate)
        {
            _capture = capture;
            _reader = reader;
        }

        AppLog.Write("CameraStart", $"{camera.Name} / {_sourceInfo}");
        RaiseDiagnostics(force: true);
    }

    public async Task StopAsync()
    {
        _stopping = true;

        MediaFrameReader? reader;
        MediaCapture? capture;
        lock (_gate)
        {
            reader = _reader;
            capture = _capture;
            _reader = null;
            _capture = null;
        }

        if (reader != null)
        {
            try
            {
                reader.FrameArrived -= OnFrameArrived;
                await reader.StopAsync();
                reader.Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Write("CameraStop", ex);
            }
        }

        capture?.Dispose();
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (_stopping) return;

        MediaFrameReference? frame = null;
        try
        {
            frame = sender.TryAcquireLatestFrame();
            if (frame?.VideoMediaFrame?.SoftwareBitmap is not { } bitmap) return;

            _frameCount++;

            if (_frameCount == 1)
            {
                _frameInfo = $"{bitmap.PixelWidth}×{bitmap.PixelHeight} {bitmap.BitmapPixelFormat}";
                AppLog.Write("CameraFrame", "首帧 " + _frameInfo + " / 源 " + _sourceInfo);
            }

            if (_frameCount % PreviewFrameInterval == 0)
            {
                RaisePreview(bitmap);
            }

            if (_frameCount % DecodeFrameInterval == 0 && Interlocked.CompareExchange(ref _decoding, 1, 0) == 0)
            {
                try
                {
                    var (pixels, width, height) = PixelHelper.CopyBgra8(bitmap, _pixels);
                    _pixels = pixels;
                    _decodeCount++;

                    var text = QrDecoder.Decode(pixels, width, height);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        CodeDetected?.Invoke(text);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _decoding, 0);
                }
            }

            if (_frameCount % DiagnosticsInterval == 0)
            {
                RaiseDiagnostics();
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            AppLog.Write("CameraFrame", ex);
            RaiseDiagnostics(force: true);
        }
        finally
        {
            frame?.Dispose();
        }
    }

    private void RaisePreview(SoftwareBitmap sourceBitmap)
    {
        try
        {
            // 交给 UI 线程的必须是独立副本，否则离开本方法就被回收了
            var copy = SoftwareBitmap.Copy(sourceBitmap);
            if (_dispatcher == null || _dispatcher.HasThreadAccess)
            {
                PreviewFrameReady?.Invoke(copy);
            }
            else
            {
                _dispatcher.TryEnqueue(() => PreviewFrameReady?.Invoke(copy));
            }
        }
        catch (Exception ex)
        {
            _lastError = "预览：" + ex.Message;
            AppLog.Write("CameraPreview", ex);
        }
    }

    private void RaiseDiagnostics(bool force = false)
    {
        var text = $"{_frameInfo} · 收帧 {_frameCount} · 解码 {_decodeCount}";
        if (!string.IsNullOrEmpty(_lastError))
        {
            text += " · " + _lastError;
        }

        try
        {
            if (_dispatcher == null || _dispatcher.HasThreadAccess)
            {
                Diagnostics?.Invoke(text);
            }
            else
            {
                _dispatcher.TryEnqueue(() => Diagnostics?.Invoke(text));
            }
        }
        catch
        {
            // ignore
        }

        if (force)
        {
            AppLog.Write("CameraDiag", text);
        }
    }

    public void Dispose()
    {
        try
        {
            _stopping = true;
            _reader?.FrameArrived -= OnFrameArrived;
            _reader?.Dispose();
            _capture?.Dispose();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _reader = null;
            _capture = null;
        }
    }
}