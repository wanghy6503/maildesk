namespace MailDesk.Presentation.Windows;

/// <summary>
/// 主視窗以外的視窗類型。同類的視窗共用一組記住的大小、最大化狀態與最後關閉的位置，保存在設定的
/// <c>&lt;類型&gt;Window</c> 區段（<see cref="SectionFor"/>）；主視窗不在這裡，它的位置在 <c>window</c> 區段。
/// </summary>
/// <remarks>對話框性質的小視窗（確認、選擇時間、選擇目的地）不屬於任何類型：它們以擁有者置中，不記憶位置。</remarks>
public static class WindowKinds
{
    /// <summary>獨立閱讀視窗，包含開啟郵件檔的視窗（兩者是同一種視窗、同樣的版面）。</summary>
    public const string Reader = "reader";

    /// <summary>獨立撰寫視窗。</summary>
    public const string Compose = "compose";

    /// <summary>檢視原始郵件。</summary>
    public const string RawMessage = "rawMessage";

    /// <summary>附件預覽。</summary>
    public const string Preview = "preview";

    /// <summary>規則的管理視窗。</summary>
    public const string Rules = "rules";

    /// <summary>寄件身分、簽名與範本的管理視窗。</summary>
    public const string ComposeManagement = "composeManagement";

    /// <summary>AI 管理視窗。</summary>
    public const string AiSettings = "aiSettings";

    /// <summary>AI 提案的清單。</summary>
    public const string AiProposals = "aiProposals";

    /// <summary>每日簡報。</summary>
    public const string DailyBriefing = "dailyBriefing";

    /// <summary>設定中心。</summary>
    public const string Settings = "settings";

    /// <summary>
    /// 類型的位置保存在設定的哪個區段：類型名稱加上 <c>Window</c>。獨立閱讀視窗因此是既有的 <c>readerWindow</c>，格式不變。
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 是空白。</exception>
    public static string SectionFor(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        return kind + "Window";
    }
}
