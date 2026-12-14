using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace QuickScan.Services;

/// <summary>WinUI 3 窗口的物理像素尺寸 / AppWindow 小工具。</summary>
public static class WindowHelper
{
    public static AppWindow GetAppWindow(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(windowId);
    }

    /// <summary>按物理像素设置窗口大小（AppWindow 用的是物理像素，不受缩放影响）。</summary>
    public static void Resize(Window window, int width, int height)
    {
        var appWindow = GetAppWindow(window);
        appWindow.Resize(new SizeInt32(width, height));
    }

    public static void Hide(Window window)
    {
        try
        {
            GetAppWindow(window).Hide();
        }
        catch (Exception ex)
        {
            AppLog.Write("WindowHide", ex);
        }
    }

    public static void Show(Window window)
    {
        try
        {
            var appWindow = GetAppWindow(window);
            appWindow.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Write("WindowShow", ex);
        }
    }
}