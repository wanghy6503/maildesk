using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.LocalArchive;

/// <summary>上傳的一個目的地：有伺服器的帳號的資料夾或標籤。</summary>
/// <param name="Account">帳號。</param>
/// <param name="AccountName">帳號的顯示名稱。</param>
/// <param name="Folder">資料夾或標籤。</param>
/// <param name="Name">資料夾或標籤的顯示名稱（有用途的是用途的名稱）。</param>
public sealed record UploadDestination(AccountId Account, string AccountName, FolderId Folder, string Name);

/// <summary>
/// 本機封存、匯入與匯出需要的對話框，由介面層以系統的檔案對話框與自己的視窗實作。對話框依附在主視窗上，不另外搶前景。
/// 只能在介面執行緒上呼叫。
/// </summary>
public interface ILocalArchiveDialogs
{
    /// <summary>選擇 EML 檔；取消時是空的。</summary>
    /// <param name="title">對話框的標題。</param>
    /// <param name="multiple">可以選擇多個檔案。</param>
    IReadOnlyList<string> ChooseEmlFiles(string title, bool multiple);

    /// <summary>選擇存檔的位置（已存在時由對話框確認取代）；取消時為 <see langword="null"/>。</summary>
    /// <param name="title">對話框的標題。</param>
    /// <param name="suggestedName">建議的檔名（含副檔名）。</param>
    /// <param name="mbox">mbox 檔；否則是 EML 檔。</param>
    string? ChooseSaveFile(string title, string suggestedName, bool mbox);

    /// <summary>選擇一個資料夾（匯出每封一個 EML 檔的位置）；取消時為 <see langword="null"/>。</summary>
    /// <param name="title">對話框的標題。</param>
    string? ChooseFolder(string title);

    /// <summary>選擇上傳的目的地；取消時為 <see langword="null"/>。</summary>
    /// <param name="destinations">可以選擇的目的地，依帳號與資料夾窗格的順序；至少一個。</param>
    Task<UploadDestination?> ChooseUploadDestinationAsync(IReadOnlyList<UploadDestination> destinations);
}
