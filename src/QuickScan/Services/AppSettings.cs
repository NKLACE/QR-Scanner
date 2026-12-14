namespace QuickScan.Services;

/// <summary>持久化到 %LOCALAPPDATA%\QuickScan\settings.json 的用户设置。</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;

    /// <summary>Ctrl + Alt + S：截屏扫码。</summary>
    public HotkeyDefinition ScreenScanHotkey { get; set; } = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x53);

    /// <summary>Ctrl + Alt + C：摄像头扫码。</summary>
    public HotkeyDefinition CameraScanHotkey { get; set; } = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x43);

    /// <summary>识别结果是链接时，用默认浏览器打开。</summary>
    public bool OpenUrlWithBrowser { get; set; } = true;

    /// <summary>识别结果是文本（或关闭了浏览器打开）时，写入剪贴板。</summary>
    public bool CopyTextToClipboard { get; set; } = true;

    /// <summary>用托盘气泡提示识别结果。</summary>
    public bool ShowTrayNotifications { get; set; } = true;

    /// <summary>扫码完成后主窗口保持隐藏（常驻后台）。</summary>
    public bool HideWindowAfterScan { get; set; } = true;
}