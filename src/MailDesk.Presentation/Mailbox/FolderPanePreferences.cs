namespace MailDesk.Presentation.Mailbox;

/// <summary>資料夾窗格的偏好，保存在設定的 <see cref="SectionName"/> 區段。帳號預設展開，只記下被收合的帳號。</summary>
public sealed record FolderPanePreferences
{
    public const string SectionName = "folderPane";

    /// <summary>收合的帳號識別碼；不存在的帳號會在下一次保存時消失。</summary>
    public IReadOnlyList<long> CollapsedAccounts { get; init; } = [];
}
