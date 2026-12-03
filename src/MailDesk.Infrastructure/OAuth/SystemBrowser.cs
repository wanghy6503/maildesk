using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>以使用者的系統預設瀏覽器開啟授權網址。測試以替身代替，整個測試過程不開啟真的瀏覽器。</summary>
public interface ISystemBrowser
{
    /// <summary>開啟 <paramref name="uri"/>。</summary>
    /// <returns>是否成功交給瀏覽器；失敗時介面請使用者複製網址自行開啟。</returns>
    bool TryOpen(Uri uri);
}

/// <summary>經由殼層開啟網址，由作業系統選擇使用者的預設瀏覽器。只接受 https 網址。</summary>
public sealed partial class ShellSystemBrowser(ILogger<ShellSystemBrowser> logger) : ISystemBrowser
{
    public bool TryOpen(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
        {
            // 殼層會執行任何登錄過的協定，只把 https 網址交給它
            throw new ArgumentException("Only https addresses are opened in the browser.", nameof(uri));
        }

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            BrowserNotOpened(logger, exception.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The system browser could not be opened ({ExceptionType}); the user can copy the authorization address instead")]
    private static partial void BrowserNotOpened(ILogger logger, string exceptionType);
}
