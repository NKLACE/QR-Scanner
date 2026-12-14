using ZXing;
using ZXing.Common;

namespace QuickScan.Services;

/// <summary>ZXing 解码封装：输入紧密排列的 BGRA32 像素（行宽 = width * 4）。</summary>
public static class QrDecoder
{
    private static readonly IDictionary<DecodeHintType, object> Hints = new Dictionary<DecodeHintType, object>
    {
        // TRY_HARDER：屏幕截图里的二维码往往很小 / 有摩尔纹，慢一点但成功率高一截
        [DecodeHintType.TRY_HARDER] = true,
        [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat>
        {
            BarcodeFormat.QR_CODE,
            BarcodeFormat.DATA_MATRIX,
            BarcodeFormat.AZTEC
        }
    };

    /// <summary>解码成功返回文本，未找到返回 null。</summary>
    public static string? Decode(byte[] bgraPixels, int width, int height)
    {
        if (bgraPixels.Length < (long)width * height * 4) return null;

        try
        {
            var source = new RGBLuminanceSource(bgraPixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
            var bitmap = new BinaryBitmap(new HybridBinarizer(source));
            var reader = new MultiFormatReader();
            var result = reader.decode(bitmap, Hints);
            return string.IsNullOrWhiteSpace(result?.Text) ? null : result!.Text;
        }
        catch (ReaderException)
        {
            // 没找到码是常态，不算错误
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Write("Decode", ex);
            return null;
        }
    }
}