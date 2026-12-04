using System.Text.Json.Serialization;

namespace MailDesk.Core.Settings;

/// <summary>閱讀區持續顯示一個討論串多久之後自動把它標為已讀。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AutoMarkReadDelay>))]
public enum AutoMarkReadDelay
{
    /// <summary>半秒；預設值。</summary>
    HalfSecond,

    /// <summary>一顯示就標為已讀。</summary>
    Immediate,

    /// <summary>兩秒。</summary>
    TwoSeconds,

    /// <summary>不自動標已讀，由使用者自己標記。</summary>
    Manual,
}

/// <summary>
/// 閱讀的偏好，保存在設定的 <see cref="SectionName"/> 區段。列舉的預設成員（數值 0）就是預設值，
/// 設定檔中缺少或無法辨識的內容都退回預設值。
/// </summary>
public sealed record ReadingPreferences
{
    public const string SectionName = "reading";

    public static ReadingPreferences Default { get; } = new();

    public AutoMarkReadDelay AutoMarkRead { get; init; }

    /// <summary>自動標已讀要等待的時間；設定為手動時為 <see langword="null"/>，表示不自動標已讀。</summary>
    [JsonIgnore]
    public TimeSpan? AutoMarkReadDelay => AutoMarkRead switch
    {
        Settings.AutoMarkReadDelay.Immediate => TimeSpan.Zero,
        Settings.AutoMarkReadDelay.HalfSecond => TimeSpan.FromSeconds(0.5),
        Settings.AutoMarkReadDelay.TwoSeconds => TimeSpan.FromSeconds(2),
        _ => null,
    };
}
