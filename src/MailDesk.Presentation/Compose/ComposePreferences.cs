using System.Text.Json.Serialization;
using MailDesk.Core.Compose;

namespace MailDesk.Presentation.Compose;

/// <summary>
/// 撰寫的偏好，保存在設定的 <see cref="SectionName"/> 區段。設定檔中缺少或無法辨識的內容都退回預設值：
/// 回覆與轉寄內嵌在閱讀區、HTML 格式、沒有預設寄件身分。
/// </summary>
public sealed record ComposePreferences
{
    public const string SectionName = "compose";

    public static ComposePreferences Default { get; } = new();

    /// <summary>回覆與轉寄開在獨立視窗，而不是內嵌在閱讀區下方。新信一律開在獨立視窗。</summary>
    public bool ReplyInNewWindow { get; init; }

    /// <summary>新草稿的格式（撰寫格式）。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<DraftFormat>))]
    public DraftFormat Format { get; init; }

    /// <summary>
    /// 預設寄件身分的識別碼：新信在跨帳號的檢視、而且有多個帳號時使用它。沒有設定時為 <see langword="null"/>，
    /// 這時新信的寄件者是空的，寄送前必須選擇（不依焦點或最近使用的帳號猜測）。
    /// </summary>
    public long? DefaultIdentity { get; init; }
}
