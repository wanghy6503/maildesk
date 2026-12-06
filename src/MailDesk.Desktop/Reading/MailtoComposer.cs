using MailDesk.Core.Compose;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 郵件中的 <c>mailto:</c> 連結開成一封新信：寄件帳號依目前檢視的帳號（跨帳號的檢視時由撰寫檢視決定），
/// 收件者、主旨與內文取自連結。撰寫的服務在第一次使用時才取得：閱讀區先於撰寫介面建立，
/// 而以範例資料啟動時沒有撰寫的服務。
/// </summary>
internal sealed class MailtoComposer(Func<IComposeLauncher?> launcher, WorkspaceContext workspace) : IMailtoComposer
{
    public async Task<bool> ComposeAsync(MailtoMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return launcher() is { } compose && await compose.NewMessageAsync(workspace.CurrentView.Account, message);
    }
}
