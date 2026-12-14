using System.Runtime.InteropServices;

namespace QuickScan.Services;

public sealed record HotkeyRegistrationResult(bool ScreenOk, bool CameraOk);

/// <summary>
/// 纯 Win32 的「后台宿主」：一个隐藏窗口 + 消息循环，同时负责
/// 1) 系统托盘图标（含右键菜单、气泡提示）
/// 2) 全局热键（RegisterHotKey）
/// 全部跑在独立线程上，因此主窗口隐藏 / 关闭都不影响常驻。
/// </summary>
public sealed class NativeShellHost : IDisposable
{
    private const string WindowClassName = "QuickScan.ShellWindow";

    private const int WM_NULL = 0x0000;
    private const int WM_DESTROY = 0x0002;
    private const int WM_CLOSE = 0x0010;
    private const int WM_COMMAND = 0x0111;
    private const int WM_HOTKEY = 0x0312;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_APP = 0x8000;
    private const int WM_TRAYICON = WM_APP + 1;
    private const int WM_RUNJOB = WM_APP + 2;

    private const int ID_TRAYICON = 1;
    private const int HOTKEY_SCREEN = 101;
    private const int HOTKEY_CAMERA = 102;

    private const int CMD_SHOW = 2001;
    private const int CMD_SCAN_SCREEN = 2002;
    private const int CMD_SCAN_CAMERA = 2003;
    private const int CMD_EXIT = 2004;

    private const int NIM_ADD = 0x00000000;
    private const int NIM_MODIFY = 0x00000001;
    private const int NIM_DELETE = 0x00000002;
    private const int NIF_MESSAGE = 0x00000001;
    private const int NIF_ICON = 0x00000002;
    private const int NIF_TIP = 0x00000004;
    private const int NIF_INFO = 0x00000010;
    private const int NIIF_INFO = 0x00000001;

    private const int MF_STRING = 0x00000000;
    private const int MF_SEPARATOR = 0x00000800;
    private const int TPM_RIGHTBUTTON = 0x0002;
    private const int TPM_RETURNCMD = 0x0100;
    private const int TPM_NONOTIFY = 0x0080;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int IDI_APPLICATION = 32512;

    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Queue<Action> _jobs = new();
    private readonly object _jobsLock = new();

    private Thread? _thread;
    private IntPtr _hwnd = IntPtr.Zero;
    private IntPtr _hInstance = IntPtr.Zero;
    private IntPtr _hIcon = IntPtr.Zero;
    private WndProcDelegate? _wndProc;
    private bool _disposed;

    /// <summary>托盘双击 / 菜单「显示主窗口」。</summary>
    public event EventHandler? ShowRequested;

    /// <summary>屏幕截屏扫码。</summary>
    public event EventHandler? ScreenScanRequested;

    /// <summary>摄像头扫码。</summary>
    public event EventHandler? CameraScanRequested;

    /// <summary>退出程序。</summary>
    public event EventHandler? ExitRequested;

    public void Start()
    {
        if (_thread != null) return;

        _thread = new Thread(ShellThreadProc)
        {
            IsBackground = true,
            Name = "QuickScan.NativeShell"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException("初始化托盘/热键宿主失败（窗口创建超时）。");
        }
        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("初始化托盘/热键宿主失败（无法创建隐藏窗口）。");
        }

        Invoke(CreateTrayIcon);
    }

    public HotkeyRegistrationResult RegisterHotkeys(HotkeyDefinition screen, HotkeyDefinition camera)
    {
        var result = new HotkeyRegistrationResult(false, false);
        if (_hwnd == IntPtr.Zero) return result;

        using var done = new ManualResetEventSlim(false);
        Invoke(() =>
        {
            result = ApplyHotkeys(screen, camera);
            done.Set();
        });
        done.Wait(TimeSpan.FromSeconds(5));
        return result;
    }

    public void ShowBalloon(string title, string message)
    {
        Invoke(() =>
        {
            if (_hwnd == IntPtr.Zero) return;
            var data = CreateIconData(NIF_INFO);
            data.szInfoTitle = Trim(title, 63);
            data.szInfo = Trim(message, 255);
            data.dwInfoFlags = NIIF_INFO;
            data.uVersion = 5000; // 气泡显示 5 秒
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        });
    }

    /// <summary>把任意委托丢到宿主线程执行（异步，不等待）。</summary>
    private void Invoke(Action action)
    {
        var hwnd = _hwnd;
        if (hwnd == IntPtr.Zero) return;

        lock (_jobsLock)
        {
            _jobs.Enqueue(action);
        }
        PostMessageW(hwnd, WM_RUNJOB, IntPtr.Zero, IntPtr.Zero);
    }

    private void ShellThreadProc()
    {
        _hInstance = GetModuleHandleW(null);
        _wndProc = WndProc;

        var wc = new WNDCLASSEXW
        {
            cbSize = Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = WindowClassName
        };
        RegisterClassExW(ref wc);

        // 隐藏的普通窗口（不用 HWND_MESSAGE，否则部分系统上托盘图标不显示）
        _hwnd = CreateWindowExW(0, WindowClassName, "QuickScan", 0,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);

        _ready.Set();

        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        UnregisterClassW(WindowClassName, _hInstance);
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_HOTKEY:
                RaiseHotkey((int)wParam);
                return IntPtr.Zero;

            case WM_TRAYICON:
                HandleTrayMessage(lParam.ToInt32());
                return IntPtr.Zero;

            case WM_RUNJOB:
                DrainJobs();
                return IntPtr.Zero;

            case WM_COMMAND:
                HandleCommand((int)(wParam.ToInt64() & 0xFFFF));
                return IntPtr.Zero;

            case WM_CLOSE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;

            case WM_DESTROY:
                Cleanup();
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void DrainJobs()
    {
        while (true)
        {
            Action? job;
            lock (_jobsLock)
            {
                if (_jobs.Count == 0) return;
                job = _jobs.Dequeue();
            }
            try { job(); }
            catch (Exception ex) { AppLog.Write("ShellJob", ex); }
        }
    }

    private void RaiseHotkey(int id)
    {
        try
        {
            if (id == HOTKEY_SCREEN) ScreenScanRequested?.Invoke(this, EventArgs.Empty);
            else if (id == HOTKEY_CAMERA) CameraScanRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Write("Hotkey", ex);
        }
    }

    private void HandleTrayMessage(int mouseMessage)
    {
        switch (mouseMessage)
        {
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
                ShowRequested?.Invoke(this, EventArgs.Empty);
                break;
            case WM_RBUTTONUP:
                ShowContextMenu();
                break;
        }
    }

    private void ShowContextMenu()
    {
        GetCursorPos(out var pt);

        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            AppendMenuW(menu, MF_STRING, CMD_SHOW, "显示主窗口");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CMD_SCAN_SCREEN, "屏幕扫码");
            AppendMenuW(menu, MF_STRING, CMD_SCAN_CAMERA, "摄像头扫码");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CMD_EXIT, "退出");

            // 弹菜单前必须先把自己设成前台，否则点外面菜单不消失
            SetForegroundWindow(_hwnd);
            var cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (cmd != 0) HandleCommand(cmd);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void HandleCommand(int command)
    {
        switch (command)
        {
            case CMD_SHOW:
                ShowRequested?.Invoke(this, EventArgs.Empty);
                break;
            case CMD_SCAN_SCREEN:
                ScreenScanRequested?.Invoke(this, EventArgs.Empty);
                break;
            case CMD_SCAN_CAMERA:
                CameraScanRequested?.Invoke(this, EventArgs.Empty);
                break;
            case CMD_EXIT:
                ExitRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void CreateTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;

        _hIcon = LoadAppIcon();
        var data = CreateIconData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        data.hIcon = _hIcon;
        data.szTip = "QuickScan 扫码助手";
        Shell_NotifyIconW(NIM_ADD, ref data);
    }

    private NOTIFYICONDATAW CreateIconData(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = ID_TRAYICON,
        uFlags = flags,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _hIcon,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private static IntPtr LoadAppIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                var count = ExtractIconExW(exePath, 0, out var large, out var small, 1);
                if (count > 0)
                {
                    if (small != IntPtr.Zero) return small;
                    if (large != IntPtr.Zero) return large;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("LoadIcon", ex);
        }
        return LoadIconW(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
    }

    private HotkeyRegistrationResult ApplyHotkeys(HotkeyDefinition screen, HotkeyDefinition camera)
    {
        if (_hwnd == IntPtr.Zero) return new HotkeyRegistrationResult(false, false);

        UnregisterHotKey(_hwnd, HOTKEY_SCREEN);
        UnregisterHotKey(_hwnd, HOTKEY_CAMERA);

        var screenOk = screen.IsValid &&
                       RegisterHotKey(_hwnd, HOTKEY_SCREEN, (uint)screen.Modifiers | MOD_NOREPEAT, screen.Key);
        var cameraOk = camera.IsValid &&
                       RegisterHotKey(_hwnd, HOTKEY_CAMERA, (uint)camera.Modifiers | MOD_NOREPEAT, camera.Key);

        AppLog.Write("Hotkeys", $"screen({screen})={screenOk} camera({camera})={cameraOk}");
        return new HotkeyRegistrationResult(screenOk, cameraOk);
    }

    private void Cleanup()
    {
        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                var data = CreateIconData(0);
                Shell_NotifyIconW(NIM_DELETE, ref data);
                UnregisterHotKey(_hwnd, HOTKEY_SCREEN);
                UnregisterHotKey(_hwnd, HOTKEY_CAMERA);
            }
            if (_hIcon != IntPtr.Zero && _hIcon != LoadIconW(IntPtr.Zero, (IntPtr)IDI_APPLICATION))
            {
                DestroyIcon(_hIcon);
            }
            _hIcon = IntPtr.Zero;
        }
        catch (Exception ex)
        {
            AppLog.Write("ShellCleanup", ex);
        }
    }

    private static string Trim(string value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= max ? value : value[..max];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            _thread?.Join(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            AppLog.Write("ShellDispose", ex);
        }
    }

    // ------------------------------------------------------------------
    // Win32 互操作
    // ------------------------------------------------------------------

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool AppendMenuW(IntPtr hMenu, int uFlags, int uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenuEx(IntPtr hMenu, int uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex,
        out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);
}