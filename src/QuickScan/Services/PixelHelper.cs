using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;

namespace QuickScan.Services;

/// <summary>把 SoftwareBitmap（摄像头帧）拷成紧密排列的 BGRA32 字节数组。</summary>
public static class PixelHelper
{
    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IMemoryBufferByteAccess
    {
        void GetBuffer(out byte* buffer, out uint capacity);
    }

    /// <summary>
    /// 复制像素。buffer 可复用上一帧的数组以减少 GC。
    /// 返回的行宽（stride）差异已处理，结果一定是 width*4 的紧凑布局。
    /// </summary>
    public static unsafe (byte[] Pixels, int Width, int Height) CopyBgra8(SoftwareBitmap bitmap, byte[]? reusable = null)
    {
        SoftwareBitmap? converted = null;
        try
        {
            var source = bitmap;
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            {
                converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                source = converted;
            }

            var width = source.PixelWidth;
            var height = source.PixelHeight;
            var rowBytes = width * 4;
            var size = rowBytes * height;

            var pixels = reusable != null && reusable.Length >= size ? reusable : new byte[size];

            using var locked = source.LockBuffer(BitmapBufferAccessMode.Read);
            using var reference = locked.CreateReference();
            ((IMemoryBufferByteAccess)reference).GetBuffer(out var data, out var capacity);

            var stride = height > 0 ? (int)(capacity / (uint)height) : rowBytes;
            if (stride < rowBytes) stride = rowBytes;

            fixed (byte* destination = pixels)
            {
                if (stride == rowBytes)
                {
                    Buffer.MemoryCopy(data, destination, size, size);
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        Buffer.MemoryCopy(data + (long)y * stride, destination + (long)y * rowBytes, rowBytes, rowBytes);
                    }
                }
            }

            return (pixels, width, height);
        }
        finally
        {
            converted?.Dispose();
        }
    }
}