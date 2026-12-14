using System.Runtime.InteropServices;

namespace QuickScan.Services;

/// <summary>
/// 直接走 Win32 剪贴板而不是 WinRT Clipboard：
/// 后台进程（窗口不可见、不在前台）时，WinRT Clipboard.SetContent 常常静默失败，
/// 而 OpenClipboard/SetClipboardData 是可靠的。
/// </summary>
public static class ClipboardHelper
{
    private const uint CF_UNICODETEXT = 13;

    public static bool SetText(string text)
    {
        if (text == null) return false;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(40);
                continue;
            }

            try
            {
                EmptyClipboard();
                var handle = Marshal.StringToHGlobalUni(text);
                // SetClipboardData 成功后内存归系统所有，不能再 FreeHGlobal
                if (SetClipboardData(CF_UNICODETEXT, handle) != IntPtr.Zero)
                {
                    return true;
                }
                Marshal.FreeHGlobal(handle);
                return false;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
}