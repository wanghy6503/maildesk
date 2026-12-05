using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>管理寄件身分、簽名與範本需要的服務。</summary>
/// <param name="Identities">寄件身分的管理。</param>
/// <param name="Signatures">簽名的管理。</param>
/// <param name="Templates">範本的管理。</param>
/// <param name="Ui">介面執行緒的同步內容；服務的變動通知轉到這裡。</param>
public sealed record ComposeManagementServices(
    IIdentityManager Identities,
    ISignatureLibrary Signatures,
    ITemplateLibrary Templates,
    SynchronizationContext Ui)
{
    /// <summary>背景工作的非預期失敗（記錄用）；預設忽略。</summary>
    public Action<Exception>? ReportFailure { get; init; }

    /// <summary>新圖片的 Content-ID 的亂數來源；預設是密碼學等級的來源。</summary>
    public RandomFill? Random { get; init; }
}
