# QuickScan 扫码助手（WinUI 3）

一个常驻系统托盘的 Windows 扫码工具：屏幕截屏扫码、摄像头扫码，识别到链接直接用默认浏览器打开，识别到文本写入剪贴板，然后自动退回后台。全局快捷键可自定义。

## 功能对照

| 需求 | 实现位置 |
| --- | --- |
| 桌面截屏扫码 | `Services/ScreenCapture.cs`（GDI BitBlt 抓整个虚拟桌面）+ `Services/QrDecoder.cs`（ZXing 解码） |
| 摄像头扫码 | `Services/CameraScanner.cs`（MediaCapture + MediaFrameReader）+ `CameraScanWindow.xaml` |
| 链接 → 默认浏览器 | `Services/ResultHandler.cs`（只放行 http/https） |
| 文本 → 剪切板 | `Services/ClipboardHelper.cs`（Win32 剪贴板，后台进程也可靠） |
| 扫完进后台 | `Services/ScanCoordinator.cs` + `AppWindow.Hide()`；关闭主窗口也只是收进托盘 |
| 常驻后台 | `Services/NativeShellHost.cs`（独立线程 + 隐藏窗口 + 消息循环） |
| 托盘图标 / 右键菜单 / 气泡 | 同上（Shell_NotifyIcon） |
| 全局快捷键（可自定义） | 同上（RegisterHotKey）+ `MainWindow` 里的录制 UI，配置存 `settings.json` |
| WinUI 界面 | `MainWindow.xaml`（设置页）、`CameraScanWindow.xaml`（预览窗口） |

## 默认快捷键

- `Ctrl + Alt + S`：屏幕扫码
- `Ctrl + Alt + C`：摄像头扫码

主界面点「修改」→ 按下新的组合（Esc 取消）。快捷键至少要有一个修饰键。注册失败（被别的软件占用）会当场提示，不会保存。

## 构建（在 Windows 上）

环境要求：

- Windows 10 19041+ / Windows 11
- .NET 8 SDK（含 `dotnet` CLI，安装 VS2022 17.10+ 时勾选「.NET 桌面开发」即可）
- Windows App SDK 通过 NuGet 自动还原，不需要单独装

一条命令出免安装版 + zip：

```powershell
cd QuickScan
.\build.ps1
```

产物：

```
dist\QuickScan-win-x64\QuickScan.exe     ← 双击即可运行（自包含，无需装 Runtime）
dist\QuickScan-win-x64.zip               ← 分发用
```

其它参数：

```powershell
.\build.ps1 -Arch x86
.\build.ps1 -Arch arm64
.\build.ps1 -Msix        # 额外尝试 MSIX 安装包（需自签名证书或开启旁加载）
```

也可以在 Visual Studio 里直接打开 `QuickScan.sln`，平台选 x64 后 F5。或者在 GitHub 上 push 后跑自带的 `.github/workflows/build.yml`，自动吐出 zip 制品。

## 使用

1. 首次运行会弹出主窗口；之后关闭窗口只是收进托盘，程序继续监听快捷键。
2. 在任意界面按 `Ctrl + Alt + S`：程序隐藏 → 抓全屏 → 找二维码 → 处理结果 → 托盘气泡提示。
3. 按 `Ctrl + Alt + C`：弹出预览窗口，把码对准摄像头，识别到就自动关窗并处理结果。
4. 托盘图标：左键/双击唤出主窗口，右键菜单有「屏幕扫码 / 摄像头扫码 / 退出」。
5. 配置与日志：
   - 设置：`%LOCALAPPDATA%\QuickScan\settings.json`
   - 日志：`%LOCALAPPDATA%\QuickScan\app.log`

## 关键实现说明

**为什么用 Win32 托盘而不是控件库**：WinUI 3 没有内置托盘图标。这里直接在隐藏窗口上用 `Shell_NotifyIcon`，不额外依赖第三方包，打包成 MSIX 也能用。

**为什么剪贴板用 P/Invoke**：`Windows.ApplicationModel.DataTransfer.Clipboard` 在「窗口不可见 / 不在前台」的常驻进程里经常静默失败，`OpenClipboard` + `SetClipboardData` 才是稳的。

**截屏为什么用 BitBlt**：`Windows.Graphics.Capture` 在打包应用里需要用户选择窗口或走 interop 拿屏幕 Item，多一道授权；BitBlt 一次抓到整个虚拟桌面（含多显示器），配合 `app.manifest` 里的 PerMonitorV2 声明，坐标就是物理像素。

**摄像头为什么用 MediaFrameReader**：桌面 WinUI 3 没有 `CaptureElement`，用帧读取器把每帧转成 `SoftwareBitmap`，既做预览又做解码，两个用途互不干扰（预览每 5 帧、解码每 2 帧，解码期间丢帧防积压）。

## 已知边界

- 屏幕扫码是全屏抓取；如果二维码被其它窗口遮挡就识别不到（想加框选区域，扩展点见下）。
- 只识别 QR / DataMatrix / Aztec；需要条码改 `QrDecoder` 里的 `POSSIBLE_FORMATS`。
- 不做开机自启。需要的话：免安装版写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，MSIX 版改用 `StartupTask`。
- 未签名的 exe 第一次运行可能被 SmartScreen 提示，点「更多信息 → 仍要运行」。
- 摄像头权限：Windows 设置 → 隐私 → 相机，允许桌面应用访问相机。

## 想继续加功能的话

- **框选区域扫码**：在 `ScanCoordinator.ScanScreenAsync` 里先弹一个全屏选区窗口，拿到 `Rect` 后再用同一套 `BITMAPINFOHEADER` + 偏移坐标 BitBlt。
- **识别历史**：`ResultHandler.Handle` 成功后往 `%LOCALAPPDATA%\QuickScan\history.json` 追加一条。
- **可切换结果行为**：`ResultHandler` 已经是纯函数（输入文本 + 设置，输出提示语），加规则只改这一个文件。