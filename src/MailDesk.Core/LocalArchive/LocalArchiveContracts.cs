using MailDesk.Core.Mailbox;

namespace MailDesk.Core.LocalArchive;

/// <summary>
/// 一個要匯入的 EML 檔：電腦上的檔案，或已經讀進記憶體的內容（例如開啟的 EML 檔視窗）。
/// </summary>
public sealed record ArchiveImportItem
{
    private ArchiveImportItem(string name, string? path, ReadOnlyMemory<byte>? content)
    {
        Name = name;
        Path = path;
        Content = content;
    }

    /// <summary>給使用者看的名稱（檔名，不含資料夾）。</summary>
    public string Name { get; }

    /// <summary>檔案的絕對路徑；內容已在記憶體中時為 <see langword="null"/>。</summary>
    public string? Path { get; }

    /// <summary>已經讀進記憶體的內容；以路徑指定時為 <see langword="null"/>，匯入時才讀取檔案。</summary>
    public ReadOnlyMemory<byte>? Content { get; }

    /// <summary>電腦上的一個檔案；匯入時以唯讀方式完整讀入後立即關閉。</summary>
    /// <exception cref="ArgumentException">路徑是空的或不是絕對路徑。</exception>
    public static ArchiveImportItem FromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!System.IO.Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The path of a message file is absolute.", nameof(path));
        }

        return new ArchiveImportItem(System.IO.Path.GetFileName(path), path, null);
    }

    /// <summary>已經讀進記憶體的內容。</summary>
    /// <param name="name">給使用者看的名稱。</param>
    /// <param name="content">原始內容。</param>
    public static ArchiveImportItem FromContent(string name, ReadOnlyMemory<byte> content)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new ArchiveImportItem(name, null, content);
    }
}

/// <summary>一個檔案匯入的結果。</summary>
public enum ArchiveImportOutcome
{
    /// <summary>匯入了。</summary>
    Imported,

    /// <summary>本機封存中已有原始內容相同的郵件；<see cref="ArchiveImportItemResult.ExistingFolder"/> 說明它在哪個資料夾。</summary>
    Duplicate,

    /// <summary>MIME 解析器認不出郵件（沒有任何郵件的標頭），略過。</summary>
    NotMail,

    /// <summary>檔案超過大小上限，略過。</summary>
    TooLarge,

    /// <summary>檔案不存在。</summary>
    NotFound,

    /// <summary>檔案無法讀取（權限、被其他程式鎖住等）。</summary>
    Unreadable,
}

/// <summary>一個檔案匯入的結果。</summary>
/// <param name="Name">檔名。</param>
/// <param name="Outcome">結果。</param>
public sealed record ArchiveImportItemResult(string Name, ArchiveImportOutcome Outcome)
{
    /// <summary>匯入或已經存在的郵件；略過的檔案為 <see langword="null"/>。</summary>
    public MessageId? Message { get; init; }

    /// <summary>匯入或已經存在的郵件所屬的討論串；略過的檔案為 <see langword="null"/>。</summary>
    public ThreadId? Thread { get; init; }

    /// <summary>重複時，已經存在的那一封所在的資料夾名稱；其他結果為 <see langword="null"/>。</summary>
    public string? ExistingFolder { get; init; }
}

/// <summary>一次匯入的結果。</summary>
/// <param name="Archive">本機封存帳號；沒有任何檔案寫入而且本機封存還不存在時為 <see langword="null"/>。</param>
/// <param name="Folder">匯入的資料夾；同上。</param>
/// <param name="Items">每個檔案的結果，依輸入的順序；取消時只有已經處理的檔案。</param>
/// <param name="Cancelled">使用者在中途取消；已經匯入的郵件保留。</param>
public sealed record ArchiveImportResult(AccountId? Archive, FolderId? Folder, IReadOnlyList<ArchiveImportItemResult> Items, bool Cancelled)
{
    public int ImportedCount => Items.Count(item => item.Outcome == ArchiveImportOutcome.Imported);

    public int DuplicateCount => Items.Count(item => item.Outcome == ArchiveImportOutcome.Duplicate);

    public int SkippedCount => Items.Count(item => item.Outcome is not (ArchiveImportOutcome.Imported or ArchiveImportOutcome.Duplicate));
}

/// <summary>第一次匯入建立本機封存時使用的名稱（介面語言的文字，由介面層提供）。</summary>
/// <param name="ArchiveName">帳號的名稱，例如「本機封存」。</param>
/// <param name="FolderName">預設資料夾的名稱，例如「匯入」。</param>
public sealed record LocalArchiveNames(string ArchiveName, string FolderName);

/// <summary>
/// 本機封存：只在這台電腦上、沒有伺服器的帳號。EML 檔匯入到它的資料夾；資料夾可以新增、重新命名與刪除（只能刪除空的），
/// 帳號可以改名。它的郵件的已讀、星號、搬移與永久刪除經由一般的郵件操作（<see cref="Operations.IMailOperations"/>）進行，
/// 只改本機資料並立即完成。所有方法都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 失敗的表示方式：檔案的問題（不存在、無法讀取、不是郵件、太大）以每個檔案的結果回報，不擲出例外；
/// 呼叫端違反前置條件（資料夾不是本機封存的資料夾、名稱是空的或重複）擲出例外。
/// </remarks>
public interface ILocalArchive
{
    /// <summary>
    /// 把 EML 檔匯入本機封存的一個資料夾。每個檔案先以 MIME 解析器驗證，不是郵件、太大、不存在或無法讀取的略過；
    /// 原始內容與本機封存中某一封相同的不重複匯入，結果說明它已在哪個資料夾。匯入的郵件是已讀的，不會被上傳。
    /// 每個檔案在自己的寫入交易中完成，取消時已經匯入的保留。
    /// </summary>
    /// <param name="items">要匯入的檔案，依處理的順序。</param>
    /// <param name="destination">本機封存的資料夾；<see langword="null"/> 時本機封存不存在就以 <paramref name="names"/> 建立它與預設資料夾並匯入那裡，已存在時匯入它最早建立的資料夾。</param>
    /// <param name="names">第一次匯入時建立帳號與預設資料夾的名稱。</param>
    /// <param name="progress">已處理的檔案數。</param>
    /// <param name="cancellationToken">在檔案之間取消。</param>
    /// <exception cref="InvalidOperationException">指定的資料夾不是本機封存的資料夾。</exception>
    Task<ArchiveImportResult> ImportAsync(
        IReadOnlyList<ArchiveImportItem> items,
        FolderId? destination,
        LocalArchiveNames names,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>新增本機封存的資料夾；本機封存還不存在時以 <paramref name="names"/> 建立它（預設資料夾之外再新增這一個）。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    /// <exception cref="InvalidOperationException">已有同名的資料夾（不分大小寫）。</exception>
    Task<FolderId> CreateFolderAsync(string name, LocalArchiveNames names, CancellationToken cancellationToken = default);

    /// <summary>重新命名本機封存的資料夾。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    /// <exception cref="InvalidOperationException">不是本機封存的資料夾，或已有同名的資料夾。</exception>
    Task RenameFolderAsync(FolderId folder, string name, CancellationToken cancellationToken = default);

    /// <summary>刪除本機封存一個空的資料夾。</summary>
    /// <exception cref="InvalidOperationException">不是本機封存的資料夾，或其中還有郵件。</exception>
    Task DeleteFolderAsync(FolderId folder, CancellationToken cancellationToken = default);

    /// <summary>改變本機封存帳號的名稱。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    /// <exception cref="InvalidOperationException">帳號不是本機封存。</exception>
    Task RenameAsync(AccountId archive, string name, CancellationToken cancellationToken = default);
}
