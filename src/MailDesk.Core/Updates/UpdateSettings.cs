namespace MailDesk.Core.Updates;

/// <summary>
/// 更新的偏好，保存在設定的 <see cref="SectionName"/> 區段。更新來源未指定時這個區段沒有作用。
/// </summary>
public sealed record UpdateSettings
{
    public const string SectionName = "updates";

    public static UpdateSettings Default { get; } = new();

    /// <summary>
    /// 啟動後與每天各檢查一次有沒有新版本；預設開啟。關閉之後只有在「關於」頁按下「檢查更新」才會檢查。
    /// 找到新版本時仍然只是告知，下載與重新啟動由使用者決定。
    /// </summary>
    public bool AutomaticCheck { get; init; } = true;
}
