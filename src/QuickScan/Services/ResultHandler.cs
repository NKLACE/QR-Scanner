using System.Diagnostics;
using System.Text.RegularExpressions;

namespace QuickScan.Services;

/// <summary>扫码结果分发：链接 → 默认浏览器；其他 → 剪贴板。</summary>
public static class ResultHandler
{
    private static readonly Regex WebUrlPrefix = new(@"^(https?://|www\.)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>处理一条扫码结果，返回给用户看的简短提示。</summary>
    public static string Handle(string rawText, AppSettings settings)
    {
        var text = rawText.Trim();
        if (text.Length == 0) return "识别结果为空。";

        if (TryNormalizeWebUrl(text, out var url))
        {
            if (settings.OpenUrlWithBrowser)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    return "已用默认浏览器打开：" + url;
                }
                catch (Exception ex)
                {
                    AppLog.Write("OpenUrl", ex);
                    if (settings.CopyTextToClipboard && ClipboardHelper.SetText(url))
                    {
                        return "打开浏览器失败，链接已复制：" + url;
                    }
                    return "打开浏览器失败：" + ex.Message;
                }
            }

            if (settings.CopyTextToClipboard)
            {
                return ClipboardHelper.SetText(url)
                    ? "已复制链接：" + Shorten(url)
                    : "复制失败（剪贴板被其他程序占用）：" + Shorten(url);
            }

            return "已识别链接：" + Shorten(url);
        }

        if (settings.CopyTextToClipboard)
        {
            return ClipboardHelper.SetText(text)
                ? "已复制到剪贴板：" + Shorten(text)
                : "复制失败（剪贴板被其他程序占用）：" + Shorten(text);
        }

        return "已识别：" + Shorten(text);
    }

    /// <summary>只接受 http/https，避免把 file:、ms-*: 之类的协议当成链接直接启动。</summary>
    public static bool TryNormalizeWebUrl(string text, out string url)
    {
        url = text;
        if (!WebUrlPrefix.IsMatch(text)) return false;

        if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + text;
            return true;
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            url = uri.ToString();
            return true;
        }

        return false;
    }

    private static string Shorten(string text, int max = 60)
    {
        var single = text.Replace("\r", " ").Replace("\n", " ");
        return single.Length <= max ? single : single[..max] + "…";
    }
}