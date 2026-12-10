using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Invites;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// 一筆待送出的意圖的內容，存在 <c>calendar_change.payload</c>（JSON）：邀請的原文、答案、事件的 <c>UID</c> 與標題（需要處理時顯示）、
/// 來源的郵件，以及加入行事曆時新資源的名稱（建立意圖時以亂數產生）。
/// </summary>
public sealed record CalendarIntentPayload(
    string Invitation,
    InviteAnswer Answer,
    string Uid,
    string Summary,
    long? Message,
    string? ResourceName)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    /// <exception cref="JsonException">內容不是這裡寫出的形式。</exception>
    public static CalendarIntentPayload Parse(string json) =>
        JsonSerializer.Deserialize<CalendarIntentPayload>(json, Options) ?? throw new JsonException("The intent payload is empty.");
}

/// <summary>意圖的種類在資料表中的名稱。投影、送出、需要處理的列表、再試一次與放棄都以種類明確分派。</summary>
public static class CalendarIntentKinds
{
    /// <summary>把邀請加入行事曆（內容是 <see cref="CalendarIntentPayload"/>）。</summary>
    public const string Add = "add";

    /// <summary>把我的回覆狀態寫回我的副本（內容是 <see cref="CalendarIntentPayload"/>）。</summary>
    public const string Answer = "answer";

    /// <summary>建立事件（內容是 <see cref="CalendarCreateIntent"/>）。</summary>
    public const string Create = "create";

    /// <summary>修改事件的欄位，只有這一次或所有的發生（內容是 <see cref="CalendarEditIntent"/>）。</summary>
    public const string Edit = "edit";

    /// <summary>刪除事件、那一次或那一次及之後（內容是 <see cref="CalendarDeleteIntent"/>）。</summary>
    public const string Delete = "delete";

    /// <summary>這一次及之後的修改：分割系列（內容是 <see cref="CalendarSplitIntent"/>）。</summary>
    public const string Split = "split";

    /// <summary>復原或重做（內容是 <see cref="CalendarRestoreIntent"/>）。</summary>
    public const string Restore = "restore";

    /// <summary>移除被取消的事件：來賓收到主辦人的取消之後（內容是 <see cref="CalendarCancelIntent"/>）。</summary>
    public const string Cancel = "cancel";

    /// <summary>事件編輯的意圖（建立、修改、刪除、分割、復原、移除被取消的事件）：投影與送出經過事件編輯的引擎。</summary>
    public static bool IsEditing(string kind) => kind is Create or Edit or Delete or Split or Restore or Cancel;
}
