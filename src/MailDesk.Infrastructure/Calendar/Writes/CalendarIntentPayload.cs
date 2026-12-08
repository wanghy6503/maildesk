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

/// <summary>意圖的種類在資料表中的名稱。</summary>
public static class CalendarIntentKinds
{
    public const string Add = "add";

    public const string Answer = "answer";
}
