using Microsoft.UI.Dispatching;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

namespace QuickScan.Services;

/// <summary>
/// 摄像头实时扫码：MediaCapture + MediaFrameReader（CPU 内存），
/// 按频率抽帧做 ZXing 解码，识别到第一张码就抛 CodeDetected。
/// </summary>
public sealed class CameraScanner : IDisposable
{
    // 每 N 帧刷新一次预览（30fps / 5 ≈ 6fps，够看又省 CPU）
    private const int PreviewFrameInterval = 5;

    // 每 N 帧解码一次
    private const int DecodeFrameInterval = 2;

    private readonly DispatcherQueue? _dispatcher;
    private readonly object _gate = new();

    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private byte[] _pixels = Array.Empty<byte>();
    private int _frameCount;
    private int _decoding;
    private volatile bool _stopping;

    public CameraScanner(DispatcherQueue? dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// <summary>预览帧。订阅方负责 Dispose 传入的 SoftwareBitmap。</summary>
    public event Action<SoftwareBitmap>? PreviewFrameReady;

    /// <summary>识别到码（在采集线程上触发，注意自己切回 UI 线程）。</summary>
    public event Action<string>? CodeDetected;

    public bool IsRunning => _reader != null;

    public async Task StartAsync()
    {
        _stopping = false;

        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        if (devices.Count == 0)
        {
            throw new InvalidOperationException("未检测到摄像头设备。");
        }

        var camera = devices.FirstOrDefault(d => d.EnclosureLocation?.Panel == Panel.Front)
                     ?? devices[0];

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

            if (_frameCount % PreviewFrameInterval == 0)
            {
                RaisePreview(bitmap);
            }

            if (_frameCount % DecodeFrameInterval != 0) return;
            if (Interlocked.Exchange(ref _decoding, 1) == 1) return;

            try
            {
                var (pixels, width, height) = PixelHelper.CopyBgra8(bitmap, _pixels);
                _pixels = pixels;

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
        catch (Exception ex)
        {
            AppLog.Write("CameraFrame", ex);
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
            AppLog.Write("CameraPreview", ex);
        }
    }

    public void Dispose()
    {
        try
        {
            _stopping = true;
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
