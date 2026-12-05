using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Folders;

/// <summary>資料夾與標籤管理給使用者看的文字：名稱的問題、伺服器的失敗與用途的名稱。</summary>
public static class FolderText
{
    /// <summary>名稱不合規則的說明，顯示在輸入框旁。</summary>
    /// <param name="problem">問題。</param>
    /// <param name="separator">帳號的階層分隔字元；名稱含有它時說明是哪一個字元。</param>
    public static string NameProblem(FolderNameProblem problem, char? separator) => problem switch
    {
        FolderNameProblem.ContainsSeparator => FolderManagementStrings.Table.Format("Name.ContainsSeparator", separator?.ToString() ?? string.Empty),
        _ => FolderManagementStrings.Table["Name." + problem],
    };

    /// <summary>
    /// 伺服器或連線的失敗；帳號沒有連線時以帳號目前的狀態說明（狀態還不知道時是一般的說明）。
    /// </summary>
    /// <param name="failure">失敗。</param>
    /// <param name="account">帳號的同步狀態；沒有時為 <see langword="null"/>。</param>
    public static string Failure(FolderCommandFailure failure, AccountStatusViewModel? account = null) =>
        failure == FolderCommandFailure.NotConnected && account?.Message is { Length: > 0 } message
            ? message
            : FolderManagementStrings.Table["Failure." + failure];

    /// <summary>可以指定的用途的名稱；<see cref="FolderRole.General"/> 是「不指定用途」。</summary>
    public static string RoleName(FolderRole role) => FolderManagementStrings.Table["Role." + role];
}
