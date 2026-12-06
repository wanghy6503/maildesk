using System.Text.Json.Serialization;

namespace MailDesk.Core.Settings;

/// <summary>清單列上可以放的快速動作。作用在該列，不是作用在選取。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuickAction>))]
public enum QuickAction
{
    Archive,

    /// <summary>移到垃圾桶；在垃圾桶的檢視中是永久刪除，需要確認。</summary>
    Delete,

    MarkJunk,

    /// <summary>依該列目前的狀態標為已讀或未讀。</summary>
    ToggleRead,

    /// <summary>依該列目前的狀態加上或移除星號。</summary>
    ToggleStar,

    RemoveFromView,

    /// <summary>開啟移動選擇器。</summary>
    Move,

    /// <summary>開啟稍後處理的時間選擇器。</summary>
    Snooze,
}

/// <summary>
/// 快速動作的偏好，保存在設定的 <see cref="SectionName"/> 區段：使用者選擇哪些動作、依什麼順序排列。
/// 設定檔中缺少或無法辨識的內容都退回預設值。
/// </summary>
public sealed record QuickActionPreferences
{
    public const string SectionName = "quickActions";

    /// <summary>一列最多顯示幾個按鈕。</summary>
    public const int Limit = 4;

    public static QuickActionPreferences Default { get; } = new();

    /// <summary>使用者選擇的動作，依顯示順序排列。</summary>
    public IReadOnlyList<QuickAction> Actions { get; init; } =
        [QuickAction.Archive, QuickAction.Delete, QuickAction.ToggleRead, QuickAction.ToggleStar];

    /// <summary>實際顯示的動作：去掉重複的，並且不超過上限。</summary>
    public IReadOnlyList<QuickAction> Resolve() => [.. Actions.Distinct().Take(Limit)];
}
