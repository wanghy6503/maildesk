namespace MailDesk.Core.Conversion;

/// <summary>
/// 台灣繁體顯示保存在設定檔的部分（區段 <see cref="SectionName"/>）：全域模式、是否已詢問第一次的選擇、保護詞清單與它的版本。
/// 帳號覆寫保存在郵件資料庫，不在這裡。設定檔中缺少或無法辨識的內容都退回預設值（不轉換、尚未詢問、沒有保護詞）。
/// </summary>
/// <remarks>只由 <see cref="IDisplayConversion"/> 的實作讀寫；其他元件經由它取得與修改，才會收到變更通知。</remarks>
public sealed record DisplayConversionSettings
{
    public const string SectionName = "displayConversion";

    public static DisplayConversionSettings Default { get; } = new();

    /// <summary>全域模式；帳號沒有覆寫時使用它。</summary>
    public ChineseConversionMode Mode { get; init; }

    /// <summary>第一次的選擇已經詢問過（不論使用者選了什麼或關閉了通知）。</summary>
    public bool FirstChoiceAsked { get; init; }

    /// <summary>保護詞，依使用者加入的順序；不含空白與重複的項目。</summary>
    public IReadOnlyList<string> ProtectedTerms { get; init; } = [];

    /// <summary>保護詞清單的版本：每次變更加一，從 0 開始。用於衍生內容的快取鍵與搜尋變體的版本。</summary>
    public int ProtectedTermsVersion { get; init; }
}
