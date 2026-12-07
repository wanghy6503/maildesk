using System.Text.Json.Serialization;
using MailDesk.Core.Compose;
using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Compose;

/// <summary>
/// 撰寫的偏好，保存在設定的 <see cref="SectionName"/> 區段。設定檔中缺少或無法辨識的內容都退回預設值：
/// 回覆與轉寄內嵌在閱讀區、HTML 格式、沒有預設寄件身分、啟用拼字檢查。
/// </summary>
/// <remarks>
/// 讀寫一律經由 <see cref="Read"/> 與 <see cref="Save"/>：撰寫的入口、AI 建立草稿與編輯器每次需要時讀取，設定中心是唯一的寫入者。
/// </remarks>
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

    /// <summary>編輯器的拼字檢查；只影響之後才開啟的撰寫檢視。設定檔中沒有這一項時是啟用。</summary>
    public bool Spellcheck { get; init; } = true;

    /// <summary>讀取撰寫的偏好；區段不存在或無法還原時是預設值。</summary>
    public static ComposePreferences Read(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Read(SectionName, Default) ?? Default;
    }

    /// <summary>保存撰寫的偏好；與目前保存的相同時不寫入。</summary>
    /// <returns>有寫入。</returns>
    public static bool Save(ISettingsStore settings, ComposePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(preferences);
        if (Read(settings) == preferences)
        {
            return false;
        }

        settings.Write(SectionName, preferences);
        return true;
    }
}
