namespace MailDesk.SyntheticMail;

/// <summary>
/// 產生合成資料集的參數。同一組參數產生的資料完全相同：所有時間都以 <see cref="Origin"/> 為準，不讀系統時間。
/// </summary>
public sealed record SyntheticMailOptions
{
    /// <summary>未指定時的基準時刻：資料中最新的郵件在它之前，最舊的在它之前約三年。</summary>
    public static readonly DateTimeOffset DefaultOrigin = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>帳號數的上限；一個資料集只需要少數帳號就能涵蓋所有帳號種類。</summary>
    public const int MaxAccounts = 16;

    /// <summary>設定檔目錄；資料庫與內容檔案區依設定檔配置放在其中。</summary>
    public required string ProfileDirectory { get; init; }

    /// <summary>郵件數（邏輯上的郵件，一封郵件可以有多份副本）。</summary>
    public int MessageCount { get; init; } = 10_000;

    /// <summary>帳號數。第一個帳號使用標籤（Gmail 型），其餘是一般 IMAP 帳號。</summary>
    public int AccountCount { get; init; } = 3;

    public int Seed { get; init; } = 1;

    /// <summary>基準時刻：郵件的收信時間分布在它之前的三年內，郵件儲存記錄的抓取時間也是它。</summary>
    public DateTimeOffset Origin { get; init; } = DefaultOrigin;

    /// <summary>一個寫入交易處理的郵件數；與歷史同步相同，約 50 封一個交易。</summary>
    public int BatchSize { get; init; } = 50;

    /// <summary>設定檔目錄已經有資料時先刪除設定檔的資料再產生；否則拒絕產生。</summary>
    public bool Overwrite { get; init; }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ProfileDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(MessageCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(AccountCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(AccountCount, MaxAccounts);
        ArgumentOutOfRangeException.ThrowIfLessThan(BatchSize, 1);
    }
}
