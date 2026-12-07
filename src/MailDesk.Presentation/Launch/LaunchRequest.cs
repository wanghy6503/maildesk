using MailDesk.Core.Compose;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Launch;

/// <summary>
/// 一次啟動（第一次啟動或轉送給既有執行個體的參數）要做的事。只由啟動參數的解析結果產生：
/// 外部輸入不會直接寄出郵件，也不會讓本機檔案成為附件。
/// </summary>
public abstract record LaunchRequest
{
    private protected LaunchRequest()
    {
    }

    /// <summary>沒有動作的要求：把主視窗帶到前面。</summary>
    public static LaunchRequest ShowMainWindow { get; } = new ShowMainWindowRequest();

    /// <summary>由已解析的選項決定要求：新信（可以帶 <c>mailto:</c> 的內容）、開啟檔案，或只是顯示主視窗。</summary>
    public static LaunchRequest From(StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MessageFile is { } file)
        {
            return new OpenMessageFileRequest(file);
        }

        if (options.Mailto is { } mailto)
        {
            return new NewMessageRequest(mailto);
        }

        return options.Compose ? new NewMessageRequest(null) : ShowMainWindow;
    }
}

/// <summary>把主視窗帶到前面（從系統匣還原、取消最小化）。</summary>
public sealed record ShowMainWindowRequest : LaunchRequest;

/// <summary>以預設的寄件身分開啟一封新信。</summary>
/// <param name="Mailto"><c>mailto:</c> 網址解析出的收件者、主旨與內文；單純的新信為 <see langword="null"/>。</param>
public sealed record NewMessageRequest(MailtoMessage? Mailto) : LaunchRequest;

/// <summary>以獨立閱讀視窗開啟電腦上的 <c>.eml</c> 檔。</summary>
/// <param name="Path">檔案的絕對路徑；檔案是否存在在開啟時才知道。</param>
public sealed record OpenMessageFileRequest(string Path) : LaunchRequest;
