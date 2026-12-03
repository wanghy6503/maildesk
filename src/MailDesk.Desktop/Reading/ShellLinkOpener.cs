using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 以殼層開啟網址，由作業系統交給使用者的預設瀏覽器；網址是殼層要開啟的項目本身，不經過命令列直譯。
/// 殼層會執行任何登錄過的協定，所以只接受 <c>http</c> 與 <c>https</c>。
/// </summary>
public sealed class ShellLinkOpener(ILogger<ShellLinkOpener> logger) : IExternalLinkOpener
{
    public bool TryOpen(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only http and https addresses are opened in the browser.", nameof(address));
        }

        try
        {
            // 百分比編碼後的網址不含空白與引號，瀏覽器收到的是單一個參數
            using Process? process = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            ReaderLog.BrowserNotOpened(logger, exception.GetType().Name);
            return false;
        }
    }
}

/// <summary>以 WPF 寫入系統剪貼簿。剪貼簿被其他程式占用時寫入失敗，不重試。</summary>
public sealed class WpfTextClipboard(ILogger<WpfTextClipboard> logger) : ITextClipboard
{
    public bool TrySetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException exception)
        {
            ReaderLog.ClipboardNotWritten(logger, exception.GetType().Name);
            return false;
        }
    }
}
